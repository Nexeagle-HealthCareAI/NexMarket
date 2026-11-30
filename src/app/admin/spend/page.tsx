'use client';

import { useCallback, useEffect, useMemo, useState } from 'react';
import { ArrowLeft, HandCoins, Plus, Settings2, Wallet } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, Modal, PageHead, Pill, Skeleton, useToast } from '@/components/crm/ui';
import { Overview } from '@/components/crm/spend/Overview';
import { ExpensesTab } from '@/components/crm/spend/ExpensesTab';
import { PeopleTab } from '@/components/crm/spend/PeopleTab';
import { ConstantTab } from '@/components/crm/spend/Constant';
import { FundForm, ProjectsTab } from '@/components/crm/spend/Projects';
import { ProjectDesk } from '@/components/crm/spend/ProjectDesk';
import { SetupTab } from '@/components/crm/spend/Setup';
import { MemberForm, PayForm, PayrollTab } from '@/components/crm/spend/Payroll';
import {
  dayText, errText, MODE, money, monthText, NATURE, PAY, rs,
  type Balance, type Data, type Expense, type Fund, type Move, type PayStatus,
} from '@/components/crm/spend/shared';

interface Member {
  agentId: string; name: string; role?: string | null; block?: string | null; onTeam: boolean; onPayroll: boolean; fromMonth?: string | null; toMonth?: string | null; note?: string | null;
  salary: number; rates: { amount: number; fromMonth: string }[]; months: { month: string; due: number; paid: number; left: number; status: PayStatus }[];
  totalDue: number; totalPaid: number; totalLeft: number; payments: Expense[]; otherTotal: number; otherByCategory: Record<string, number>; other: Expense[];
  categories: { key: string; label: string }[];
}
interface PersonDetail { agentId: string; name: string; balance: Balance; settle: { kind: 'given' | 'returned'; amount: number } | null; moves: Move[]; expenses: Expense[]; funds?: Fund[]; manager?: boolean }

const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
/** Colours for the original kinds, for places that only get a kind's key. */
const COLOR: Record<string, string> = { agents: '#0a72d6', food: '#d9822b', petrol: '#7b3fe4', stay: '#b45309', banner: '#0f8a5f', digital: '#c2185b', rent: '#0e7490', other: '#6b7280' };

/** What a person's balance means, in words. */
function BalanceText({ b }: { b: Balance }) {
  if (b.net > 0) return <Pill tone="warn">Holds {rs(b.holds)}</Pill>;
  if (b.net < 0) return <Pill tone="bad">We owe {rs(b.owed)}</Pill>;
  return <Pill tone="ok">Settled</Pill>;
}

type Tab = 'overview' | 'expenses' | 'people' | 'projects' | 'team' | 'fixed' | 'setup';
type Range = 'today' | 'week' | 'month' | 'last30' | 'quarter' | 'custom';
const TABS: { key: Exclude<Tab, 'setup'>; label: string }[] = [
  { key: 'overview', label: 'Overview' }, { key: 'expenses', label: 'Expenses' }, { key: 'people', label: 'People and cash' },
  { key: 'projects', label: 'Projects' }, { key: 'team', label: 'Team and salaries' }, { key: 'fixed', label: 'Fixed costs' },
];
/** Tab names used before the reorganisation, still sent by notes and older links. */
const OLD_TAB: Record<string, Tab> = { work: 'expenses', constant: 'fixed', analytics: 'overview' };
const RANGES: [Range, string][] = [['today', 'Today'], ['week', 'Last 7 days'], ['month', 'This month'], ['last30', 'Last 30 days'], ['quarter', 'Last 90 days'], ['custom', 'Pick dates']];

/**
 * Marketing spend, in the order people use it: an overview (how much, what it brought, what needs someone now), the
 * expenses, who holds the money, projects, the team's salaries and the fixed costs. Kinds of spend and money managers sit
 * behind Settings.
 */
export default function SpendPage() {
  const [range, setRange] = useState<Range>('month');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [data, setData] = useState<Data | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [tab, setTabState] = useState<Tab>('overview');
  const setTab = (t: string) => setTabState(OLD_TAB[t] ?? (t as Tab));
  const [noBill, setNoBill] = useState(false);
  const [toast, showToast] = useToast();
  const [form, setForm] = useState<{ edit?: Expense; day?: string; projectId?: string } | null>(null);
  const [move, setMove] = useState<{ agentId?: string; kind?: 'given' | 'returned'; amount?: number } | null>(null);
  const [fund, setFund] = useState<{ projectId?: string } | null>(null);
  const [moneyOpen, setMoneyOpen] = useState(false);
  const [reject, setReject] = useState<Expense | null>(null);
  const [bill, setBill] = useState<Expense | null>(null);
  const [person, setPerson] = useState<string | null>(null);
  const [project, setProjectState] = useState<{ id: string; mode?: 'in' | 'out' } | null>(null);
  const setProject = (id: string | null, mode?: 'in' | 'out') => { setProjectState(id ? { id, mode } : null); if (id) { setTabState('projects'); window.scrollTo({ top: 0 }); } };
  // Opened from a health camp (?project=…): go straight to that project. ?tab=… opens a tab.
  useEffect(() => {
    const sp = new URLSearchParams(window.location.search);
    const id = sp.get('project');
    const t0 = sp.get('tab');
    const t = setTimeout(() => {
      if (id) { setProjectState({ id }); setTabState('projects'); }
      else if (t0) setTabState(OLD_TAB[t0] ?? (t0 as Tab));
    }, 0);
    return () => clearTimeout(t);
  }, []);
  const [busyId, setBusyId] = useState<string | null>(null);
  const [member, setMember] = useState<string | null>(null);
  const [teamKey, setTeamKey] = useState(0);

  const span = useMemo(() => {
    const now = new Date();
    if (range === 'today') return { f: iso(now), t: iso(now) };
    if (range === 'week') { const s = new Date(now); s.setDate(s.getDate() - 6); return { f: iso(s), t: iso(now) }; }
    if (range === 'month') return { f: iso(new Date(now.getFullYear(), now.getMonth(), 1)), t: iso(now) };
    if (range === 'last30') { const s = new Date(now); s.setDate(s.getDate() - 29); return { f: iso(s), t: iso(now) }; }
    if (range === 'quarter') { const s = new Date(now); s.setDate(s.getDate() - 89); return { f: iso(s), t: iso(now) }; }
    return { f: from, t: to };
  }, [range, from, to]);
  const load = useCallback(async () => {
    if (!span.f || !span.t) return;
    try { setData(await crm.get<Data>(`/api/v1/spend?from=${span.f}&to=${span.t}`)); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [span.f, span.t]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);
  const label = useMemo(() => Object.fromEntries((data?.categories ?? []).map((c) => [c.key, c.label])) as Record<string, string>, [data]);
  const done = (msg: string) => { showToast(msg); setForm(null); setMove(null); setReject(null); setFund(null); setTeamKey((k) => k + 1); void load(); };
  const decide = async (e: Expense, approve: boolean, reason?: string) => {
    setBusyId(e.id);
    try { await crm.post(`/api/v1/spend/${e.id}/decide`, { approve, reason }); done(approve ? `Approved ${rs(e.amount)} for ${e.agentName ?? 'them'}.` : `Not approved. ${e.agentName ?? 'They'} will see why.`); }
    catch (err) { showToast(errText(err)); } finally { setBusyId(null); }
  };
  const remove = async (e: Expense) => {
    if (!window.confirm(`Take ${rs(e.amount)} (${label[e.category] ?? e.category}, ${dayText(e.spentOn)}) out of the totals? It is kept in the records, not deleted.`)) return;
    setBusyId(e.id);
    try { await crm.post(`/api/v1/spend/${e.id}/remove`); done('Taken out of the totals.'); } catch (err) { showToast(errText(err)); } finally { setBusyId(null); }
  };
  if (error && !data) return <main className="crm-page"><PageHead title="Marketing spend" /><ErrorBox message={error} onRetry={load} /></main>;
  if (!data) return <main className="crm-page"><PageHead title="Marketing spend" /><Skeleton h={520} /></main>;
  const editable = data.me.canHandle;
  const showsRange = tab === 'overview' || tab === 'expenses' || tab === 'people';
  const badge = (t: Tab) => t === 'expenses' && data.waiting.length > 0 ? <span className="an-count" aria-label={`${data.waiting.length} waiting for approval`}>{data.waiting.length}</span>
    : t === 'fixed' && data.commitments.overdueCount > 0 ? <span className="an-count is-bad" aria-label={`${data.commitments.overdueCount} overdue`}>{data.commitments.overdueCount}</span>
    : t === 'team' && (data.commitments.salaryLeftEarlier > 0) ? <span className="an-count is-bad" aria-label="Salaries owed from earlier months">!</span> : null;
  return (
    <main className="crm-page">
      <PageHead title="Marketing spend" sub={data.me.isManager
        ? 'You are a money manager: record money received, give the team money, approve what they spend and pay the regular costs.'
        : 'What marketing costs, who holds the money, and what it brought.'}>
        {editable && <button type="button" className="crm-btn is-secondary" onClick={() => setMoneyOpen(true)}><HandCoins size={16} aria-hidden /> Record money in or out</button>}
        {editable && <button type="button" className="crm-btn" onClick={() => setForm({})}><Plus size={16} aria-hidden /> Add expense</button>}
        {data.me.canSetup && <button type="button" className="crm-btn is-secondary sp2-gear" aria-label="Settings: kinds of spend and money managers" title="Kinds of spend and money managers" aria-pressed={tab === 'setup'} onClick={() => setTabState('setup')}><Settings2 size={16} aria-hidden /></button>}
      </PageHead>
      <div className="sp2-bar">
        {tab === 'setup' ? (
          <button type="button" className="wa-link" onClick={() => setTabState('overview')}><ArrowLeft size={14} aria-hidden /> Back to Marketing spend</button>
        ) : (
          <div className="crm-tabs ms-tabs" role="tablist" aria-label="Marketing spend views">
            {TABS.map((t) => (
              <button key={t.key} type="button" role="tab" className="crm-tab" aria-selected={tab === t.key} onClick={() => { setTabState(t.key); setNoBill(false); if (t.key === 'projects') setProjectState(null); }}>
                {t.label}{badge(t.key)}
              </button>
            ))}
          </div>
        )}
        {showsRange && (
          <div className="sp2-range">
            <label className="sp2-range-l">Showing
              <select className="crm-input ms-sel" value={range} onChange={(e) => { const k = e.target.value as Range; if (k === 'custom') { setFrom(data.from); setTo(data.to); } setRange(k); }}>
                {RANGES.map(([k, l]) => <option key={k} value={k}>{l}</option>)}
              </select>
            </label>
            {range === 'custom' ? (
              <span className="ms-dates">
                <label className="crm-sr" htmlFor="ms-from">From</label>
                <input id="ms-from" className="crm-input" type="date" value={from} max={to || data.today} onChange={(e) => setFrom(e.target.value)} />
                <span aria-hidden>to</span>
                <label className="crm-sr" htmlFor="ms-to">To</label>
                <input id="ms-to" className="crm-input" type="date" value={to} min={from} max={data.today} onChange={(e) => setTo(e.target.value)} />
              </span>
            ) : <span className="crm-sub">{dayText(data.from)} – {dayText(data.to)}</span>}
          </div>
        )}
      </div>

      {tab === 'overview' && <Overview data={data} go={setTab} openProject={(id) => setProject(id)} openMember={setMember}
        onSettle={(p) => setMove({ agentId: p.agentId, kind: 'given', amount: p.balance.owed })} onNoBill={() => { setNoBill(true); setTabState('expenses'); }} />}
      {tab === 'expenses' && <ExpensesTab key={noBill ? 'nobill' : 'all'} data={data} editable={editable} busyId={busyId} noBillStart={noBill}
        onApprove={(e) => void decide(e, true)} onReject={setReject} onCorrect={(e) => setForm({ edit: e })} onRemove={(e) => void remove(e)} onBill={setBill}
        onProject={(id) => setProject(id)} onPerson={setPerson} onMember={setMember} />}
      {tab === 'people' && <PeopleTab data={data} editable={editable} onPerson={setPerson} onMove={setMove} />}
      {tab === 'projects' && (project
        ? <ProjectDesk key={`${project.id}-${project.mode ?? ''}`} id={project.id} startMode={project.mode} data={data} canHandle={editable} onBack={() => setProject(null)}
            onChanged={() => { setTeamKey((k) => k + 1); void load(); }} toast={showToast} onBill={setBill} />
        : <ProjectsTab data={data} canHandle={editable} onOpen={(id, mode) => setProject(id, mode)} onAddFund={(id) => setFund({ projectId: id })} toast={showToast} refreshKey={teamKey} />)}
      {tab === 'fixed' && <ConstantTab data={data} canHandle={editable} toast={showToast} onChanged={() => void load()} refreshKey={teamKey} />}
      {tab === 'team' && <PayrollTab key={teamKey} editable={editable} modes={data.modes} onOpen={setMember} toast={showToast} onChanged={() => void load()} />}
      {tab === 'setup' && <SetupTab data={data} toast={showToast} onChanged={() => void load()} />}

      {moneyOpen && (
        <Modal title="Record money in or out" onClose={() => setMoneyOpen(false)}>
          <div className="sp2-choose">
            <button type="button" onClick={() => { setMoneyOpen(false); setFund({}); }}><HandCoins size={20} aria-hidden /><strong>Money received</strong><span>From the hospital, a sponsor or a partner, into the organisation&apos;s account or to a person.</span></button>
            <button type="button" onClick={() => { setMoneyOpen(false); setMove({}); }}><Wallet size={20} aria-hidden /><strong>Give money or take it back</strong><span>An advance to someone on the team, or what they return.</span></button>
          </div>
        </Modal>
      )}
      {member && <MemberView agentId={member} editable={editable} modes={data.modes} onClose={() => setMember(null)} toast={showToast} onChanged={() => { setTeamKey((k) => k + 1); void load(); }} onBill={setBill} />}
      {form && <ExpenseForm data={data} edit={form.edit} day={form.day} projectId={form.projectId} onClose={() => setForm(null)} onSaved={done} />}
      {move && <MoveForm data={data} start={move} onClose={() => setMove(null)} onSaved={done} />}
      {fund && <FundForm data={data} projectId={fund.projectId} onClose={() => setFund(null)} onSaved={done} />}
      {reject && <RejectForm e={reject} label={label[reject.category] ?? reject.category} onClose={() => setReject(null)} onReject={(reason) => void decide(reject, false, reason)} />}
      {bill && <BillView e={bill} onClose={() => setBill(null)} />}
      {person && <PersonView agentId={person} label={label} editable={editable} onClose={() => setPerson(null)} onMove={(m) => { setPerson(null); setMove(m); }} onChanged={() => void load()} toast={showToast} />}
      {toast}
    </main>
  );
}

/** Add an expense, or correct one: day, amount, kind (constant or variable), project, what it was for, who paid. */
function ExpenseForm({ data, edit, day, projectId, onClose, onSaved }: { data: Data; edit?: Expense; day?: string; projectId?: string; onClose: () => void; onSaved: (m: string) => void }) {
  const open = data.categories.filter((k) => !k.archived || k.key === edit?.category);
  const [spentOn, setSpentOn] = useState(edit?.spentOn ?? day ?? data.today);
  const [category, setCategory] = useState(edit?.category ?? (open.find((k) => k.key === 'food') ?? open.find((k) => k.nature === 'variable') ?? open[0])?.key ?? 'other');
  const [amount, setAmount] = useState(edit ? String(edit.amount) : '');
  const [note, setNote] = useState(edit?.note ?? '');
  const [project, setProject] = useState(edit?.projectId ?? projectId ?? '');
  const [paidBy, setPaidBy] = useState<'office' | 'person'>(edit?.paidBy ?? (data.me.isManager && !data.me.canSetup ? 'person' : 'office'));
  const [agentId, setAgentId] = useState(edit?.agentId ?? (data.me.isManager && !data.me.canSetup ? data.me.agentId : ''));
  const [forId, setForId] = useState(edit?.paidBy === 'office' ? edit.forAgentId ?? '' : '');
  const isSalary = !!edit?.salaryMonth;
  const isConstantPay = !!edit?.recurringId;
  const [file, setFile] = useState<File | null>(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const fromAgent = !!edit?.fromApp;
  const k = open.find((x) => x.key === category);

  const save = async () => {
    const n = money(amount);
    if (n == null) { setErr('Write the amount in rupees.'); return; }
    if (paidBy === 'person' && !agentId) { setErr('Pick the person who paid.'); return; }
    setBusy(true); setErr(null);
    try {
      const body = {
        spentOn, category, amount: n, note, paidBy, agentId: paidBy === 'person' ? agentId : null, forAgentId: paidBy === 'office' ? forId || null : null,
        projectId: project || (edit?.projectId ? '00000000-0000-0000-0000-000000000000' : null),
      };
      const saved = edit ? await crm.put<Expense>(`/api/v1/spend/${edit.id}`, body) : await crm.post<Expense>('/api/v1/spend', body);
      if (file) { const f = new FormData(); f.append('file', file); await crm.upload(`/api/v1/spend/${saved.id}/bill`, f); }
      onSaved(edit ? 'Saved.' : `Added ${rs(n)} for ${dayText(spentOn)}.`);
    } catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  };

  const chips = (nat: 'constant' | 'variable') => {
    const list = open.filter((x) => x.nature === nat && x.key !== 'agents');
    if (!list.length) return null;
    return (
      <div className="ms-kindgroup">
        <span className="ms-kindgroup-l"><i style={{ background: NATURE[nat].color }} aria-hidden />{NATURE[nat].label}</span>
        <div className="crm-chips">{list.map((c) => <button key={c.key} type="button" className="crm-chip" aria-pressed={category === c.key} onClick={() => setCategory(c.key)}><i className="ms-dot" style={{ background: c.color }} aria-hidden />{c.label}</button>)}</div>
      </div>
    );
  };

  return (
    <Modal title={edit ? 'Correct expense' : 'Add expense'} onClose={onClose} actions={<>
      <button type="button" className="crm-btn is-secondary" onClick={onClose} disabled={busy}>Cancel</button>
      <button type="button" className="crm-btn" onClick={() => void save()} disabled={busy}>{busy ? 'Saving…' : edit ? 'Save' : 'Add expense'}</button>
    </>}>
      <div className="ms-form">
        <div className="ms-two">
          <label className="crm-field">Day<input className="crm-input" type="date" value={spentOn} max={data.today} onChange={(e) => setSpentOn(e.target.value)} /></label>
          <label className="crm-field">Amount (₹)<input className="crm-input" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value.replace(/[^0-9.]/g, ''))} placeholder="e.g. 450" /></label>
        </div>
        {isSalary ? <p className="crm-sub" style={{ margin: 0 }}>Salary payment to {edit!.forAgentName} for {monthText(edit!.salaryMonth)}.</p>
          : isConstantPay ? <p className="crm-sub" style={{ margin: 0 }}>A constant payment ({data.categories.find((x) => x.key === edit!.category)?.label ?? edit!.category}). Change the payment itself in Constant payments.</p> : (
          <fieldset className="ms-set"><legend>Kind</legend>
            {chips('variable')}
            {chips('constant')}
            <p className="crm-sub" style={{ margin: '6px 0 0' }}>{k ? `${k.label} is a ${k.nature} cost.` : ''} Need another kind? Add it in Setup. A cost due every month is easier as a constant payment.</p>
          </fieldset>
        )}
        {data.projects.some((p) => p.status === 'active' || p.id === project) && (
          <label className="crm-field">Project (optional)
            <select className="crm-input" value={project} onChange={(e) => setProject(e.target.value)}>
              <option value="">Not in a project</option>
              {data.projects.filter((p) => p.status === 'active' || p.id === project).map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
            </select>
          </label>
        )}
        <label className="crm-field">What it was for (optional)<input className="crm-input" value={note} maxLength={500} onChange={(e) => setNote(e.target.value)} placeholder={category === 'petrol' ? 'e.g. bike to Amour and back' : 'A few words'} /></label>
        {isSalary ? null : fromAgent ? <p className="crm-sub" style={{ margin: 0 }}>Paid by {edit!.agentName} (sent from the app).</p> : (
          <fieldset className="ms-set"><legend>Who paid</legend>
            <div className="crm-chips">
              <button type="button" className="crm-chip" aria-pressed={paidBy === 'office'} onClick={() => setPaidBy('office')}>The organisation, directly</button>
              <button type="button" className="crm-chip" aria-pressed={paidBy === 'person'} onClick={() => setPaidBy('person')}>A person (from money they hold, or their pocket)</button>
            </div>
            {paidBy === 'person' && (
              <label className="crm-field" style={{ marginTop: 10 }}>Person
                <select className="crm-input" value={agentId} onChange={(e) => setAgentId(e.target.value)}>
                  <option value="">Pick a person</option>
                  {data.staff.map((s) => <option key={s.agentId} value={s.agentId}>{s.name}{data.managers.includes(s.agentId) ? ' (money manager)' : ''} · {s.agentId}</option>)}
                </select>
              </label>
            )}
            {paidBy === 'office' && (
              <label className="crm-field" style={{ marginTop: 10 }}>Spent on (optional)
                <select className="crm-input" value={forId} onChange={(e) => setForId(e.target.value)}>
                  <option value="">Nobody in particular</option>
                  {data.staff.map((s) => <option key={s.agentId} value={s.agentId}>{s.name} · {s.agentId}</option>)}
                </select>
              </label>
            )}
            <p className="crm-sub" style={{ margin: '8px 0 0' }}>{paidBy === 'person' ? 'It comes off the money they hold; if they hold none, we owe it to them.' : 'It counts in the spend and in nobody’s balance. Pick a person to see it under their name, e.g. their petrol or stay.'}</p>
          </fieldset>
        )}
        <label className="crm-field">Photo of the bill (optional){edit?.hasBill ? ' · replaces the one already there' : ''}
          <input className="crm-input" type="file" accept="image/jpeg,image/png,image/webp" onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
        </label>
        {err && <p className="ms-err" role="alert">{err}</p>}
      </div>
    </Modal>
  );

}

/** Money handed to a person (an advance, or settling what we owe them) or handed back by them; from the organisation or a money manager's funds. */
function MoveForm({ data, start, onClose, onSaved }: { data: Data; start: { agentId?: string; kind?: 'given' | 'returned'; amount?: number }; onClose: () => void; onSaved: (m: string) => void }) {
  const managerOnly = data.me.isManager && !data.me.canSetup;
  const [agentId, setAgentId] = useState(start.agentId ?? '');
  const [kind, setKind] = useState<'given' | 'returned'>(start.kind ?? 'given');
  const [amount, setAmount] = useState(start.amount ? String(start.amount) : '');
  const [on, setOn] = useState(data.today);
  const [mode, setMode] = useState('cash');
  const [note, setNote] = useState('');
  const [fromWho, setFromWho] = useState(managerOnly ? data.me.agentId : data.me.isManager ? data.me.agentId : 'org');
  const [project, setProject] = useState('');
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const who = data.people.find((p) => p.agentId === agentId);
  const name = data.staff.find((s) => s.agentId === agentId)?.name ?? who?.name ?? '';
  const managers = data.people.filter((p) => p.manager);
  const mgr = managers.find((m) => m.agentId === fromWho);
  const n = Number(amount);
  const after = who && Number.isFinite(n) && n > 0 ? who.balance.net + (kind === 'given' ? n : -n) : null;

  const save = async () => {
    if (!agentId) { setErr('Pick the person.'); return; }
    const v = money(amount);
    if (v == null) { setErr('Write the amount in rupees.'); return; }
    setBusy(true); setErr(null);
    try {
      await crm.post('/api/v1/spend/moves', { agentId, kind, amount: v, on, mode, note, from: fromWho, projectId: project || null });
      onSaved(kind === 'given' ? `${rs(v)} given to ${name}${mgr ? ` from ${mgr.name}'s funds` : ''}. They are told.` : `${rs(v)} taken back from ${name}${mgr ? ` to ${mgr.name}` : ''}.`);
    } catch (e) { setErr(errText(e)); } finally { setBusy(false); }
  };

  return (
    <Modal title={kind === 'given' ? 'Give money to a person' : 'Money taken back from a person'} onClose={onClose} actions={<>
      <button type="button" className="crm-btn is-secondary" onClick={onClose} disabled={busy}>Cancel</button>
      <button type="button" className="crm-btn" onClick={() => void save()} disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
    </>}>
      <div className="ms-form">
        <div className="crm-chips" role="group" aria-label="Which way the money went">
          <button type="button" className="crm-chip" aria-pressed={kind === 'given'} onClick={() => setKind('given')}>We gave them money</button>
          <button type="button" className="crm-chip" aria-pressed={kind === 'returned'} onClick={() => setKind('returned')}>They gave money back</button>
        </div>
        <label className="crm-field">Person
          <select className="crm-input" value={agentId} onChange={(e) => setAgentId(e.target.value)}>
            <option value="">Pick a person</option>
            {data.staff.filter((s) => s.agentId !== fromWho).map((s) => <option key={s.agentId} value={s.agentId}>{s.name} · {s.agentId}</option>)}
          </select>
        </label>
        {who && <p className="crm-sub" style={{ margin: 0 }}>Now: {who.balance.net > 0 ? `holds ${rs(who.balance.holds)}` : who.balance.net < 0 ? `we owe ${rs(who.balance.owed)}` : 'settled'}{after !== null ? ` → after this: ${after > 0 ? `holds ${rs(after)}` : after < 0 ? `we owe ${rs(-after)}` : 'settled'}` : ''}</p>}
        {managerOnly ? (
          <p className="crm-sub" style={{ margin: 0 }}>{kind === 'given' ? 'From the money you hold' : 'Back to you'}{mgr ? `: you hold ${rs(Math.max(0, mgr.balance.net))} now.` : '.'}</p>
        ) : managers.length > 0 && (
          <label className="crm-field">{kind === 'given' ? 'Whose money' : 'Given back to'}
            <select className="crm-input" value={fromWho} onChange={(e) => setFromWho(e.target.value)}>
              <option value="org">The organisation</option>
              {managers.map((m) => <option key={m.agentId} value={m.agentId}>{m.name} (holds {rs(Math.max(0, m.balance.net))})</option>)}
            </select>
          </label>
        )}
        {mgr && kind === 'given' && Number.isFinite(n) && n > mgr.balance.net && <p className="ms-warn" role="status">{mgr.name} holds only {rs(Math.max(0, mgr.balance.net))}. Record the funds they received first, or the difference shows as owed to them.</p>}
        <div className="ms-two">
          <label className="crm-field">Amount (₹)<input className="crm-input" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value.replace(/[^0-9.]/g, ''))} placeholder="e.g. 2000" /></label>
          <label className="crm-field">Day<input className="crm-input" type="date" value={on} max={data.today} onChange={(e) => setOn(e.target.value)} /></label>
        </div>
        {data.projects.some((p) => p.status === 'active') && (
          <label className="crm-field">For the project (optional)
            <select className="crm-input" value={project} onChange={(e) => setProject(e.target.value)}>
              <option value="">No particular project</option>
              {data.projects.filter((p) => p.status === 'active').map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
            </select>
          </label>
        )}
        <fieldset className="ms-set"><legend>How</legend>
          <div className="crm-chips">{data.modes.map((m) => <button key={m} type="button" className="crm-chip" aria-pressed={mode === m} onClick={() => setMode(m)}>{MODE[m] ?? m}</button>)}</div>
        </fieldset>
        <label className="crm-field">Note (optional)<input className="crm-input" value={note} maxLength={300} onChange={(e) => setNote(e.target.value)} placeholder={kind === 'given' ? 'e.g. advance for the Amour camp week' : 'e.g. unspent advance'} /></label>
        {err && <p className="ms-err" role="alert">{err}</p>}
      </div>
    </Modal>
  );
}

function RejectForm({ e, label, onClose, onReject }: { e: Expense; label: string; onClose: () => void; onReject: (reason: string) => void }) {
  const [reason, setReason] = useState('');
  return (
    <Modal title="Why not?" onClose={onClose} actions={<>
      <button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button>
      <button type="button" className="crm-btn" disabled={!reason.trim()} onClick={() => onReject(reason.trim())}>Reject</button>
    </>}>
      <p className="crm-sub" style={{ margin: 0 }}>{rs(e.amount)} · {label} · {e.agentName} · {dayText(e.spentOn, true)}</p>
      <label className="crm-field">Reason (they see this in the app)<input className="crm-input" value={reason} maxLength={300} onChange={(ev) => setReason(ev.target.value)} placeholder="e.g. No bill, or already paid by the office" /></label>
    </Modal>
  );
}

function BillView({ e, onClose }: { e: Expense; onClose: () => void }) {
  const [url, setUrl] = useState<string | null>(null);
  const [err, setErr] = useState<string | null>(null);
  useEffect(() => {
    let made: string | null = null, live = true;
    crm.blob(`/api/v1/spend/${e.id}/bill`).then((b) => { if (!live) return; made = URL.createObjectURL(b); setUrl(made); }).catch(() => { if (live) setErr('The bill photo could not be opened.'); });
    return () => { live = false; if (made) URL.revokeObjectURL(made); };
  }, [e.id]);
  return (
    <Modal title={`Bill · ${rs(e.amount)}`} onClose={onClose} wide>
      {err ? <p className="ms-err" role="alert">{err}</p> : !url ? <Skeleton h={320} /> : (
        // eslint-disable-next-line @next/next/no-img-element -- a private photo read through the API as a blob
        <img src={url} alt={`Bill for ${rs(e.amount)}${e.agentName ? ` from ${e.agentName}` : ''}`} className="ms-bill" />
      )}
    </Modal>
  );
}

/** One person's account: funds they received, money given to them or by them, money returned, and every expense of theirs. */
function PersonView({ agentId, label, editable, onClose, onMove, onChanged, toast }: {
  agentId: string; label: Record<string, string>; editable: boolean; onClose: () => void;
  onMove: (m: { agentId: string; kind: 'given' | 'returned'; amount?: number }) => void; onChanged: () => void; toast: (m: string) => void;
}) {
  const [d, setD] = useState<PersonDetail | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const load = useCallback(async () => { try { setD(await crm.get<PersonDetail>(`/api/v1/spend/people/${encodeURIComponent(agentId)}`)); } catch (e) { setErr(friendlyError(e)); } }, [agentId]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);
  const removeMove = async (m: Move) => {
    if (!window.confirm(`Take this ${rs(m.amount)} entry out of the balances? It is kept in the records, not deleted.`)) return;
    try { await crm.post(`/api/v1/spend/moves/${m.id}/remove`); toast('Taken out of the balance.'); await load(); onChanged(); } catch (e) { toast(errText(e)); }
  };
  type Line = { key: string; day: string; text: string; sub?: string; amount: number; sign: 1 | -1 | 0; move?: Move };
  const lines: Line[] = d ? [
    ...(d.funds ?? []).map((f): Line => ({ key: `f${f.id}`, day: f.on, text: `Funds received from ${f.source}`, sub: [f.mode ? MODE[f.mode] : null, f.note].filter(Boolean).join(' · '), amount: f.amount, sign: 1 })),
    ...d.moves.map((m): Line => {
      const mine = m.agentId === agentId;
      return mine
        ? { key: `m${m.id}`, day: m.on, text: m.kind === 'given' ? `Money given${m.fromAgentName ? ` by ${m.fromAgentName}` : ''}` : `Money returned${m.fromAgentName ? ` to ${m.fromAgentName}` : ''}`, sub: [m.mode ? MODE[m.mode] : null, m.note, `by ${m.createdByName}`].filter(Boolean).join(' · '), amount: m.amount, sign: m.kind === 'given' ? 1 : -1, move: m }
        : { key: `m${m.id}`, day: m.on, text: m.kind === 'given' ? `Handed to ${m.agentName}` : `${m.agentName} gave back`, sub: [m.mode ? MODE[m.mode] : null, m.note].filter(Boolean).join(' · '), amount: m.amount, sign: m.kind === 'given' ? -1 : 1, move: m };
    }),
    ...d.expenses.map((e): Line => ({ key: `e${e.id}`, day: e.spentOn, text: `Spent · ${label[e.category] ?? e.category}`, sub: [e.note, e.status === 'pending' ? 'waiting for approval' : e.status === 'rejected' ? `not approved: ${e.rejectReason ?? ''}` : null].filter(Boolean).join(' · '), amount: e.amount, sign: e.status === 'approved' ? -1 : 0 })),
  ].sort((a, b) => b.day.localeCompare(a.day)) : [];

  return (
    <Modal title={d ? `${d.name}${d.manager ? ' · money manager' : ''}` : 'Account'} onClose={onClose} wide actions={d && editable ? <>
      {d.settle?.kind === 'given' && <button type="button" className="crm-btn" onClick={() => onMove({ agentId, kind: 'given', amount: d.settle!.amount })}>Settle {rs(d.settle.amount)}</button>}
      {d.settle?.kind === 'returned' && !d.manager && <button type="button" className="crm-btn is-secondary" onClick={() => onMove({ agentId, kind: 'returned', amount: d.settle!.amount })}>Took back {rs(d.settle.amount)}</button>}
      <button type="button" className="crm-btn is-secondary" onClick={() => onMove({ agentId, kind: 'given' })}>Give money</button>
    </> : undefined}>
      {err ? <ErrorBox message={err} /> : !d ? <Skeleton h={300} /> : (
        <>
          <div className="ms-acct">
            {(d.balance.received ?? 0) > 0 && <div><span className="crm-sub">Funds received</span><strong>{rs(d.balance.received)}</strong></div>}
            <div><span className="crm-sub">Given to them</span><strong>{rs(d.balance.given)}</strong></div>
            {(d.balance.handedOut ?? 0) > 0 && <div><span className="crm-sub">Handed to the team</span><strong>{rs((d.balance.handedOut ?? 0) - (d.balance.handedBack ?? 0))}</strong></div>}
            <div><span className="crm-sub">Returned</span><strong>{rs(d.balance.returned)}</strong></div>
            <div><span className="crm-sub">Spent (approved)</span><strong>{rs(d.balance.spent)}</strong></div>
            <div><span className="crm-sub">Balance</span><BalanceText b={d.balance} /></div>
          </div>
          {d.balance.pending > 0 && <p className="crm-sub" style={{ margin: 0 }}>{rs(d.balance.pending)} more is waiting for approval and not counted yet.</p>}
          {lines.length === 0 ? <Empty title="Nothing yet" /> : (
            <div className="crm-table-wrap">
              <table className="crm-table">
                <thead><tr><th scope="col">Day</th><th scope="col">What</th><th scope="col" className="wb-num">Amount</th>{editable && <th scope="col"><span className="crm-sr">Actions</span></th>}</tr></thead>
                <tbody>
                  {lines.map((l) => (
                    <tr key={l.key}>
                      <td style={{ whiteSpace: 'nowrap' }}>{dayText(l.day)}</td>
                      <td>{l.text}{l.sub && <span className="crm-cell-sub" style={{ display: 'block' }}>{l.sub}</span>}</td>
                      <td className="wb-num">{l.sign === 0 ? <span className="crm-sub">{rs(l.amount)}</span> : <strong>{l.sign > 0 ? '+' : '−'}{rs(l.amount)}</strong>}</td>
                      {editable && <td className="wb-num">{l.move && <button type="button" className="wa-link" onClick={() => void removeMove(l.move!)}>Entered by mistake</button>}</td>}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </>
      )}
    </Modal>
  );
}

/** One team member in full: salary over time, every month, every payment, and what else was spent on them. */
function MemberView({ agentId, editable, modes, onClose, toast, onChanged, onBill }: { agentId: string; editable: boolean; modes: string[]; onClose: () => void; toast: (m: string) => void; onChanged: () => void; onBill: (e: Expense) => void }) {
  const [d, setD] = useState<Member | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [pay, setPay] = useState<{ month: string; due: number; paid: number } | null>(null);
  const [change, setChange] = useState(false);
  const load = useCallback(async () => { try { setD(await crm.get<Member>(`/api/v1/spend/team/${encodeURIComponent(agentId)}`)); } catch (e) { setErr(friendlyError(e)); } }, [agentId]);
  useEffect(() => { const x = setTimeout(() => void load(), 0); return () => clearTimeout(x); }, [load]);
  const today = new Date(); const todayIso = iso(today); const thisMonth = todayIso.slice(0, 7);
  const done = (m: string) => { toast(m); setPay(null); setChange(false); void load(); onChanged(); };
  const takeOut = async (e: Expense) => {
    if (!window.confirm(`Take this ${rs(e.amount)} payment out? It is kept in the records, not deleted.`)) return;
    try { await crm.post(`/api/v1/spend/${e.id}/remove`); done('Taken out.'); } catch (x) { toast(errText(x)); }
  };
  const off = async () => {
    if (!d || !window.confirm(`Take ${d.name} off the payroll after ${monthText(thisMonth)}? Their record and payments are kept.`)) return;
    try { await crm.post(`/api/v1/spend/team/${encodeURIComponent(agentId)}/off`, { lastMonth: thisMonth }); done(`${d.name} is off the payroll after ${monthText(thisMonth)}.`); } catch (x) { toast(errText(x)); }
  };
  const lab = Object.fromEntries((d?.categories ?? []).map((c) => [c.key, c.label])) as Record<string, string>;

  if (pay && d) return <PayForm agentId={agentId} name={d.name} month={pay.month} due={pay.due} paid={pay.paid} today={todayIso} modes={modes} onClose={() => setPay(null)} onSaved={done} />;
  if (change && d) return <MemberForm fixed={{ agentId, name: d.name }} salary={d.salary || undefined} thisMonth={thisMonth} onClose={() => setChange(false)} onSaved={done} />;

  return (
    <Modal title={d?.name ?? 'Person'} onClose={onClose} wide actions={d && editable ? <>
      {d.onPayroll && <button type="button" className="crm-btn is-secondary" onClick={() => void off()}>Take off the payroll</button>}
      <button type="button" className="crm-btn is-secondary" onClick={() => setChange(true)}>{d.onPayroll ? 'Change salary' : d.onTeam ? 'Put back on the payroll' : 'Add to the team'}</button>
      {d.onTeam && <button type="button" className="crm-btn" onClick={() => { const m = d.months.find((x) => x.left > 0) ?? d.months[0]; setPay(m ? { month: m.month, due: m.due, paid: m.paid } : { month: thisMonth, due: d.salary, paid: 0 }); }}><Wallet size={15} aria-hidden /> Pay salary</button>}
    </> : undefined}>
      {err ? <ErrorBox message={err} /> : !d ? <Skeleton h={320} /> : (
        <>
          <p className="crm-sub" style={{ margin: 0 }}>{d.agentId}{d.block ? ` · ${d.block}` : ''}{d.onTeam ? (d.onPayroll ? ` · on the payroll since ${monthText(d.fromMonth)}` : ` · off the payroll after ${monthText(d.toMonth)}`) : ' · not on the marketing payroll'}{d.note ? ` · ${d.note}` : ''}</p>
          <div className="ms-acct">
            <div><span className="crm-sub">Salary now</span><strong>{d.salary ? `${rs(d.salary)} a month` : '—'}</strong></div>
            <div><span className="crm-sub">Salary paid, all time</span><strong>{rs(d.totalPaid)}</strong></div>
            <div><span className="crm-sub">Salary still to pay</span><strong>{rs(d.totalLeft)}</strong></div>
            <div><span className="crm-sub">Other costs, all time</span><strong>{rs(d.otherTotal)}</strong></div>
          </div>
          {d.rates.length > 1 && <p className="crm-sub" style={{ margin: 0 }}>Salary over time: {d.rates.map((r) => `${rs(r.amount)} from ${monthText(r.fromMonth)}`).join(' · ')}</p>}

          {d.onTeam && (
            <>
              <h3 className="ms-h3">Month by month</h3>
              <div className="crm-table-wrap">
                <table className="crm-table">
                  <thead><tr><th scope="col">Month</th><th scope="col" className="wb-num">Salary</th><th scope="col" className="wb-num">Paid</th><th scope="col" className="wb-num">Left</th><th scope="col">Status</th>{editable && <th scope="col"><span className="crm-sr">Pay</span></th>}</tr></thead>
                  <tbody>
                    {d.months.map((m) => (
                      <tr key={m.month}>
                        <td style={{ whiteSpace: 'nowrap' }}>{monthText(m.month)}</td>
                        <td className="wb-num">{rs(m.due)}</td><td className="wb-num">{rs(m.paid)}</td>
                        <td className="wb-num">{m.left ? <strong>{rs(m.left)}</strong> : <span className="crm-sub">—</span>}</td>
                        <td><Pill tone={PAY[m.status].tone}>{PAY[m.status].label}</Pill></td>
                        {editable && <td className="wb-num">{m.left > 0 && <button type="button" className="wa-link" style={{ whiteSpace: 'nowrap' }} onClick={() => setPay({ month: m.month, due: m.due, paid: m.paid })}>Pay {rs(m.left)}</button>}</td>}
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>

              <h3 className="ms-h3">Salary payments · {d.payments.length}</h3>
              {d.payments.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>No payment recorded yet.</p> : (
                <div className="crm-table-wrap">
                  <table className="crm-table">
                    <thead><tr><th scope="col">Paid on</th><th scope="col">For</th><th scope="col">How</th><th scope="col" className="wb-num">Amount</th>{editable && <th scope="col"><span className="crm-sr">Actions</span></th>}</tr></thead>
                    <tbody>
                      {d.payments.map((e) => (
                        <tr key={e.id}>
                          <td style={{ whiteSpace: 'nowrap' }}>{dayText(e.spentOn, true)}</td>
                          <td>{monthText(e.salaryMonth)}{e.note && <span className="crm-cell-sub" style={{ display: 'block' }}>{e.note}</span>}</td>
                          <td>{e.payMode ? MODE[e.payMode] ?? e.payMode : <span className="crm-sub">—</span>}<span className="crm-cell-sub" style={{ display: 'block' }}>by {e.createdByName}</span></td>
                          <td className="wb-num"><strong>{rs(e.amount)}</strong></td>
                          {editable && <td className="wb-num"><button type="button" className="wa-link" style={{ whiteSpace: 'nowrap' }} onClick={() => void takeOut(e)}>Entered by mistake</button></td>}
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </>
          )}

          <h3 className="ms-h3">Other costs on them · {rs(d.otherTotal)}</h3>
          {d.other.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>Nothing yet. Their petrol, food, stay and the like show here when an expense is tagged to them.</p> : (
            <>
              <div className="crm-chips">{Object.entries(d.otherByCategory).sort((a, b) => b[1] - a[1]).map(([k, v]) => <span key={k} className="ms-cat-name ms-costchip"><i style={{ background: COLOR[k] }} aria-hidden />{lab[k] ?? k} {rs(v)}</span>)}</div>
              <div className="crm-table-wrap">
                <table className="crm-table">
                  <thead><tr><th scope="col">Day</th><th scope="col">Kind</th><th scope="col">For</th><th scope="col">Paid by</th><th scope="col" className="wb-num">Amount</th><th scope="col">Bill</th></tr></thead>
                  <tbody>
                    {d.other.map((e) => (
                      <tr key={e.id} className={e.status === 'rejected' ? 'ms-rejected' : undefined}>
                        <td style={{ whiteSpace: 'nowrap' }}>{dayText(e.spentOn)}</td>
                        <td><span className="ms-cat-name"><i style={{ background: COLOR[e.category] }} aria-hidden />{lab[e.category] ?? e.category}</span></td>
                        <td>{e.note || <span className="crm-sub">—</span>}{e.status !== 'approved' && <span className="crm-cell-sub" style={{ display: 'block' }}>{e.status === 'pending' ? 'waiting for approval' : `not approved: ${e.rejectReason ?? ''}`}</span>}</td>
                        <td>{e.paidBy === 'person' ? 'Themselves' : 'Organisation'}</td>
                        <td className="wb-num">{e.status === 'approved' ? <strong>{rs(e.amount)}</strong> : <span className="crm-sub">{rs(e.amount)}</span>}</td>
                        <td>{e.hasBill ? <button type="button" className="wa-link" onClick={() => onBill(e)}>See bill</button> : <span className="crm-sub">—</span>}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </>
          )}
        </>
      )}
    </Modal>
  );
}
